using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Egodystonic.TinyFFR;
using Egodystonic.TinyFFR.Assets.Meshes;
using Egodystonic.TinyFFR.World;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>Unity-style additions: camera access / projection for the WPF overlay, hide / lock, async art groups,
/// level collision overlay, map item events.</summary>
public sealed partial class ViewportHost
{
	// ------------------------------------------------------------------ camera + projection

	public Camera Camera => _camera;

	public System.Windows.FrameworkElement? SceneElement => _sceneViewRef;

	private int _projectionSignX;

	/// <summary>World point to scene-view DIP coordinates. False when behind the camera.</summary>
	public bool WorldToView(Vector3 world, out Point p)
	{
		p = default;
		System.Windows.FrameworkElement? el = _sceneViewRef;
		if (el == null || el.ActualWidth < 2 || el.ActualHeight < 2)
		{
			return false;
		}
		double w = el.ActualWidth;
		double h = el.ActualHeight;
		Vector3 cam = new Vector3(_camera.Position.X, _camera.Position.Y, _camera.Position.Z);
		Vector3 fwd = Vector3.Normalize(new Vector3(_camera.ViewDirection.X, _camera.ViewDirection.Y, _camera.ViewDirection.Z));
		Vector3 upHint = new Vector3(_camera.UpDirection.X, _camera.UpDirection.Y, _camera.UpDirection.Z);
		Vector3 right = Vector3.Cross(fwd, upHint);
		if (right.LengthSquared() < 1E-8f)
		{
			right = Vector3.UnitX;
		}
		right = Vector3.Normalize(right);
		Vector3 up = Vector3.Normalize(Vector3.Cross(right, fwd));
		if (_projectionSignX == 0)
		{
			_projectionSignX = CalibrateProjection(right);
		}
		Vector3 d = world - cam;
		float z = Vector3.Dot(d, fwd);
		float aspect = (float)(w / h);
		float sx;
		float sy;
		if (_camera.ProjectionType == CameraProjectionType.Orthographic)
		{
			float hh = _camera.OrthographicHeight * 0.5f;
			sx = Vector3.Dot(d, right) / (hh * aspect);
			sy = Vector3.Dot(d, up) / hh;
		}
		else
		{
			if (z < 0.05f)
			{
				return false;
			}
			float tanV = MathF.Tan(_camera.VerticalFieldOfView.Radians * 0.5f);
			sx = Vector3.Dot(d, right) / (z * tanV * aspect);
			sy = Vector3.Dot(d, up) / (z * tanV);
		}
		p = new Point((0.5 + 0.5 * sx * _projectionSignX) * w, (0.5 - 0.5 * sy) * h);
		return true;
	}

	/// <summary>Camera basis captured once per frame so thousands of points project without re-deriving it (Collision edit).</summary>
	public sealed class FastProjector
	{
		public Vector3 Cam, Fwd, Right, Up;
		public double W, H;
		public bool Ortho;
		public float InvX, InvY, OrthoX, OrthoY;
		public int Sign;

		/// <summary>False when behind the camera.</summary>
		public bool Project(Vector3 world, out double x, out double y)
		{
			Vector3 d = world - Cam;
			float z = Vector3.Dot(d, Fwd);
			float sx, sy;
			if (Ortho)
			{
				sx = Vector3.Dot(d, Right) * OrthoX;
				sy = Vector3.Dot(d, Up) * OrthoY;
			}
			else
			{
				if (z < 0.05f)
				{
					x = y = 0;
					return false;
				}
				float iz = 1f / z;
				sx = Vector3.Dot(d, Right) * iz * InvX;
				sy = Vector3.Dot(d, Up) * iz * InvY;
			}
			x = (0.5 + 0.5 * sx * Sign) * W;
			y = (0.5 - 0.5 * sy) * H;
			return true;
		}
	}

	public FastProjector? GetFastProjector()
	{
		System.Windows.FrameworkElement? el = _sceneViewRef;
		if (el == null || el.ActualWidth < 2 || el.ActualHeight < 2)
		{
			return null;
		}
		double w = el.ActualWidth, h = el.ActualHeight;
		Vector3 fwd = Vector3.Normalize(new Vector3(_camera.ViewDirection.X, _camera.ViewDirection.Y, _camera.ViewDirection.Z));
		Vector3 upHint = new Vector3(_camera.UpDirection.X, _camera.UpDirection.Y, _camera.UpDirection.Z);
		Vector3 right = Vector3.Cross(fwd, upHint);
		if (right.LengthSquared() < 1E-8f)
		{
			right = Vector3.UnitX;
		}
		right = Vector3.Normalize(right);
		Vector3 up = Vector3.Normalize(Vector3.Cross(right, fwd));
		if (_projectionSignX == 0)
		{
			_projectionSignX = CalibrateProjection(right);
		}
		float aspect = (float)(w / h);
		FastProjector p = new FastProjector { Cam = new Vector3(_camera.Position.X, _camera.Position.Y, _camera.Position.Z), Fwd = fwd, Right = right, Up = up, W = w, H = h, Sign = _projectionSignX };
		if (_camera.ProjectionType == CameraProjectionType.Orthographic)
		{
			float hh = _camera.OrthographicHeight * 0.5f;
			p.Ortho = true;
			p.OrthoX = 1f / (hh * aspect);
			p.OrthoY = 1f / hh;
		}
		else
		{
			float tanV = MathF.Tan(_camera.VerticalFieldOfView.Radians * 0.5f);
			p.InvX = 1f / (tanV * aspect);
			p.InvY = 1f / tanV;
		}
		return p;
	}

	/// <summary>Which way "right" maps to screen x, measured once with a renderer ray (no GPU readback).</summary>
	private int CalibrateProjection(Vector3 right)
	{
		try
		{
			System.Windows.FrameworkElement? el = _sceneViewRef;
			if (el == null)
			{
				return 1;
			}
			var (_, dir) = RayFromSurface((int)(el.ActualWidth * 0.9), (int)(el.ActualHeight * 0.5));
			int sign = Vector3.Dot(dir, right) >= 0f ? 1 : -1;
			Log.Info($"Overlay projection calibrated (x sign {sign}).");
			return sign;
		}
		catch
		{
			return 1;
		}
	}

	public int ProjectionSignX => _projectionSignX == 0 ? 1 : _projectionSignX;

	public void ResetProjectionCalibration()
	{
		_projectionSignX = 0;
	}

	// ------------------------------------------------------------------ hide / lock (hierarchy eye + lock)

	private readonly HashSet<Spawner> _hiddenSpawners = new HashSet<Spawner>();

	private readonly HashSet<Spawner> _lockedSpawners = new HashSet<Spawner>();

	public bool IsSpawnerHidden(Spawner s) => _hiddenSpawners.Contains(s);

	public bool IsSpawnerLocked(Spawner s) => _lockedSpawners.Contains(s);

	public void SetSpawnerHidden(Spawner s, bool hidden)
	{
		if (!_markers.TryGetValue(s, out var entry))
		{
			return;
		}
		if (hidden && _hiddenSpawners.Add(s))
		{
			DropSkin(s);
			_scene.Remove(entry.Instance);
			_gizmo.RemoveSelectable(entry.Instance);
		}
		else if (!hidden && _hiddenSpawners.Remove(s))
		{
			_scene.Add(entry.Instance);
			if (!_lockedSpawners.Contains(s))
			{
				_gizmo.AddSelectable(entry.Instance);
			}
			PaintMarker(s, entry.Instance, MarkerColor(s));
		}
	}

	public void SetSpawnerLocked(Spawner s, bool locked)
	{
		if (!_markers.TryGetValue(s, out var entry))
		{
			return;
		}
		if (locked && _lockedSpawners.Add(s))
		{
			if (!_hiddenSpawners.Contains(s))
			{
				_gizmo.RemoveSelectable(entry.Instance);
			}
		}
		else if (!locked && _lockedSpawners.Remove(s))
		{
			if (!_hiddenSpawners.Contains(s))
			{
				_gizmo.AddSelectable(entry.Instance);
			}
		}
	}

	private void ForgetSpawnerFlags(Spawner s)
	{
		_hiddenSpawners.Remove(s);
		_lockedSpawners.Remove(s);
	}

	public void SetMapItemHidden(MapItem item, bool hidden)
	{
		if (item.Hidden == hidden)
		{
			return;
		}
		item.Hidden = hidden;
		foreach (ModelInstance inst in item.Instances)
		{
			try
			{
				if (hidden)
				{
					_scene.Remove(inst);
				}
				else
				{
					_scene.Add(inst);
				}
			}
			catch (Exception ex)
			{
				Log.Warn("Hide/show failed: " + ex.Message);
				return;
			}
		}
		if (hidden && _mapSel.Contains(item))
		{
			SetMapSelection(_mapSel.Where(x => !ReferenceEquals(x, item)).ToList(), ReferenceEquals(_selectedMapItem, item) ? null : _selectedMapItem, false);
		}
	}

	/// <summary>Raised (UI thread) for every newly registered level geometry item (the hierarchy batches them).</summary>
	public event Action<MapItem>? MapItemAdded;

	private void RaiseMapItemAdded(MapItem item)
	{
		MapItemAdded?.Invoke(item);
	}

	/// <summary>Moves a level geometry item's preview (render only, editor-side; the saved level does not change).</summary>
	public void PreviewMapItemTransform(MapItem item, Matrix4x4 world)
	{
		foreach (ModelInstance inst in item.Instances)
		{
			inst.SetWorldMatrixWithoutUpdatingTransform(in world);
		}
	}

	// ------------------------------------------------------------------ level item transform ("Enable editing"): instance matrix + the collision that goes with it

	/// <summary>Sets the item's world matrix: every rendered instance of it moves NOW, its picking bounds follow.</summary>
	public void SetMapItemWorld(MapItem item, Matrix4x4 world)
	{
		item.Transform = world;
		PreviewMapItemTransform(item, world);
		var (lmin, lmax, _) = LocalBoundsOf(item.Meshes);
		Vector3 wmin = new Vector3(float.MaxValue);
		Vector3 wmax = new Vector3(float.MinValue);
		for (int i = 0; i < 8; i++)
		{
			Vector3 corner = new Vector3((i & 1) == 0 ? lmin.X : lmax.X, (i & 2) == 0 ? lmin.Y : lmax.Y, (i & 4) == 0 ? lmin.Z : lmax.Z);
			Vector3 w = Vector3.Transform(corner, world);
			wmin = Vector3.Min(wmin, w);
			wmax = Vector3.Max(wmax, w);
		}
		item.BoundsMin = wmin;
		item.BoundsMax = wmax;
	}

	/// <summary>Local bounding box of the item's meshes (the oriented box the pipeline's obb_of uses for the collision).</summary>
	public (Vector3 Min, Vector3 Max) MapItemLocalBounds(MapItem item)
	{
		var (lmin, lmax, _) = LocalBoundsOf(item.Meshes);
		return (lmin, lmax);
	}

	/// <summary>Indices of the collision triangles of a level that lie wholly inside the item's oriented box (current transform, + margin) and are not in 'claimed' (same rule as level_edit.py obb_of; the pipeline additionally closes the selection to whole primitives).</summary>
	public List<int> CollisionInsideItem(string level, MapItem item, Matrix4x4 world, float margin, HashSet<int>? claimed = null)
	{
		List<int> r = new List<int>();
		var ct = CollisionOf(level);
		if (!ct.HasValue || !Matrix4x4.Invert(world, out Matrix4x4 inv))
		{
			return r;
		}
		var (lo, hi) = MapItemLocalBounds(item);
		Vector3 wlo = new Vector3(float.MaxValue), whi = new Vector3(float.MinValue);
		for (int c = 0; c < 8; c++)
		{
			Vector3 w = Vector3.Transform(new Vector3((c & 1) == 0 ? lo.X : hi.X, (c & 2) == 0 ? lo.Y : hi.Y, (c & 4) == 0 ? lo.Z : hi.Z), world);
			wlo = Vector3.Min(wlo, w);
			whi = Vector3.Max(whi, w);
		}
		lo -= new Vector3(margin);
		hi += new Vector3(margin);
		wlo -= new Vector3(margin);
		whi += new Vector3(margin);
		float ybot = float.MaxValue;                     // level_edit _tri_sel_obb keep_floor: up-facing triangles within 0.4 m of the box bottom are floor, not prop
		for (int c = 0; c < 8; c++)
		{
			ybot = MathF.Min(ybot, Vector3.Transform(new Vector3((c & 1) == 0 ? lo.X : hi.X, (c & 2) == 0 ? lo.Y : hi.Y, (c & 4) == 0 ? lo.Z : hi.Z), world).Y);
		}
		float[] t = ct.Value.Tris;
		for (int i = 0; i < ct.Value.Count; i++)
		{
			int o = i * 9;
			if (claimed != null && claimed.Contains(i))
			{
				continue;
			}
			bool ok = true;
			for (int v = 0; v < 3 && ok; v++)
			{
				Vector3 p = new Vector3(t[o + 3 * v], t[o + 3 * v + 1], t[o + 3 * v + 2]);
				ok = p.X >= wlo.X && p.Y >= wlo.Y && p.Z >= wlo.Z && p.X <= whi.X && p.Y <= whi.Y && p.Z <= whi.Z;
				if (ok)
				{
					Vector3 q = Vector3.Transform(p, inv);
					ok = q.X >= lo.X && q.Y >= lo.Y && q.Z >= lo.Z && q.X <= hi.X && q.Y <= hi.Y && q.Z <= hi.Z;
				}
			}
			if (ok)
			{
				Vector3 a0 = new Vector3(t[o], t[o + 1], t[o + 2]), a1 = new Vector3(t[o + 3], t[o + 4], t[o + 5]), a2 = new Vector3(t[o + 6], t[o + 7], t[o + 8]);
				Vector3 nrm = Vector3.Cross(a1 - a0, a2 - a0);
				if (MathF.Abs(nrm.Y) > 0.6f * MathF.Max(nrm.Length(), 1E-12f) && MathF.Max(a0.Y, MathF.Max(a1.Y, a2.Y)) <= ybot + 0.4f)
				{
					continue;
				}
				r.Add(i);
			}
		}
		return r;
	}

	private readonly List<ModelInstance> _follow = new List<ModelInstance>();

	/// <summary>The collision triangles idx of a level as a separate orange overlay that SetCollisionFollow moves live (the cyan overlay keeps the old place until the drag is kept).</summary>
	public void BeginCollisionFollow(string level, IReadOnlyList<int> idx)
	{
		EndCollisionFollow();
		AddCollisionFollow(level, idx);
	}

	public void AddCollisionFollow(string level, IReadOnlyList<int> idx)
	{
		var ct = CollisionOf(level);
		if (!ct.HasValue || idx.Count == 0)
		{
			return;
		}
		const int Chunk = 30000;
		for (int s = 0; s < idx.Count; s += Chunk)
		{
			int n = Math.Min(Chunk, idx.Count - s);
			float[] sub = new float[n * 9];
			for (int k = 0; k < n; k++)
			{
				Array.Copy(ct.Value.Tris, idx[s + k] * 9, sub, k * 9, 9);
			}
			Mesh? mesh = BuildCollisionBandMesh(sub, 0, n, level + "-follow", 0.03f);
			if (!mesh.HasValue)
			{
				continue;
			}
			_collisionMeshes.Add(mesh.Value);
			ModelInstance inst = _factory.ObjectBuilder.CreateModelInstance(mesh.Value, null, null, null, null, (level + "-follow").AsSpan());
			inst.Shade(DefaultMaterialShadingStyle.Plain3D);
			inst.Paint(ColorVect.FromRgb24(0xFF9F2E));
			_scene.Add(inst);
			_follow.Add(inst);
		}
	}

	public void SetCollisionFollow(Matrix4x4 delta)
	{
		foreach (ModelInstance inst in _follow)
		{
			inst.PlaceAt(in delta);
		}
	}

	public void EndCollisionFollow()
	{
		foreach (ModelInstance inst in _follow)
		{
			try
			{
				_scene.Remove(inst);
				inst.Dispose();
			}
			catch
			{
			}
		}
		_follow.Clear();
	}

	/// <summary>Keeps a collision move: transforms the triangles idx of a level in place (the picking / snapping data) and redraws the chunks of the cyan overlay that hold them.</summary>
	public void TransformCollisionTris(string level, IReadOnlyList<int> idx, Matrix4x4 m)
	{
		var ct = CollisionOf(level);
		if (!ct.HasValue || idx.Count == 0)
		{
			return;
		}
		float[] t = ct.Value.Tris;
		foreach (int i in idx)
		{
			for (int v = 0; v < 3; v++)
			{
				int o = i * 9 + 3 * v;
				Vector3 p = Vector3.Transform(new Vector3(t[o], t[o + 1], t[o + 2]), m);
				t[o] = p.X; t[o + 1] = p.Y; t[o + 2] = p.Z;
			}
		}
		_surfaceDirty = true;
		if (!_collisionInstances.TryGetValue(level, out List<ModelInstance>? list))
		{
			return;
		}
		const int TrisPerChunk = 30000;
		int chunks = (ct.Value.Count + TrisPerChunk - 1) / TrisPerChunk;
		if (list.Count != chunks)
		{
			AddCollisionLevel(level, t, ct.Value.Count);
			return;
		}
		foreach (int c in idx.Select(i => i / TrisPerChunk).Distinct())
		{
			int start = c * TrisPerChunk;
			Mesh? mesh = BuildCollisionBandMesh(t, start, Math.Min(TrisPerChunk, ct.Value.Count - start), level + "-collision");
			if (mesh.HasValue)
			{
				_collisionMeshes.Add(mesh.Value);
				list[c].SetMesh(mesh.Value);
			}
		}
	}

	// ------------------------------------------------------------------ async art groups

	/// <summary>Serializes archive extraction / parsing (Ndarc writes to a shared cache).</summary>
	internal static readonly object ArtGroupIoLock = new object();

	private readonly HashSet<string> _artGroupPending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private readonly Queue<string> _artGroupQueue = new Queue<string>();

	private bool _artGroupWorkerRunning;

	/// <summary>(art groups still loading, name being loaded or "").</summary>
	public event Action<int, string>? ArtGroupLoadProgress;

	public int ArtGroupsLoading => _artGroupPending.Count;

	/// <summary>CPU half of an art group load (extract + parse), safe on a worker thread.</summary>
	/// <summary>The art group's meshes from the game archives (thread safe; the Project window previews use it).</summary>
	public static List<MeshData> LoadArtMeshes(string artGroup, string gameMain)
	{
		List<MeshData> d = LoadArtGroupMeshData(artGroup, gameMain);
		ResolveArtMaterials(artGroup, d, gameMain);
		return d;
	}

	private static List<MeshData> LoadArtGroupMeshData(string artGroup, string gameMain)
	{
		if (LevelPrefabs.IsArt(artGroup))
		{
			lock (ArtGroupIoLock)
			{
				return LevelPrefabs.LoadMeshes(LevelPrefabs.NameOf(artGroup));
			}
		}
		List<MeshData> result = new List<MeshData>();
		lock (ArtGroupIoLock)
		{
			List<string> parts = LookDictionaries.GetLookParts(artGroup) ?? new List<string> { artGroup };
			foreach (string part in parts)
			{
				if (LookDictionaries.LocalArt.TryGetValue(part, out (string Pak, string Inner) local))
				{
					PackageContent lc = PackageReader.ParsePackage(File.ReadAllBytes(local.Pak));
					if (lc?.MeshGroups?.FirstOrDefault(x => x.Name.Replace("pmCollection0.", "") == local.Inner) is { } lg)
					{
						result.AddRange(lg.Meshes);
					}
					continue;
				}
				string pkg = LookDictionaries.FindPackageByArtGroup(part);
				if (pkg == null)
				{
					// map kit: art that is not in the game archives (the satchel bag) lives in resources/art-extra/<name>.pak
					string extra = Path.Combine(AppPaths.ResourcesDirectory, "art-extra", part + ".pak");
					if (File.Exists(extra))
					{
						PackageContent ec = PackageReader.ParsePackage(File.ReadAllBytes(extra));
						MeshGroupData? eg = ec?.MeshGroups?.FirstOrDefault(x => x.Name.Replace("pmCollection0.", "") == part);
						if (eg != null)
						{
							result.AddRange(eg.Meshes);
						}
					}
					continue;
				}
				PackageContent content = PackageReader.ParsePackage(Ndarc.FindAndExtractActor(pkg, gameMain));
				if (content?.MeshGroups == null)
				{
					continue;
				}
				foreach (MeshGroupData g in content.MeshGroups)
				{
					if (g.Name.Replace("pmCollection0.", "") == part)
					{
						result.AddRange(g.Meshes);
						break;
					}
				}
			}
		}
		return result;
	}

	/// <summary>Queues an art group for background loading; the marker shows the placeholder until the mesh arrives.</summary>
	private void QueueArtGroupLoad(string artGroup)
	{
		if (!_artGroupPending.Add(artGroup))
		{
			return;
		}
		_artGroupQueue.Enqueue(artGroup);
		ArtGroupLoadProgress?.Invoke(_artGroupPending.Count, artGroup);
		if (!_artGroupWorkerRunning)
		{
			_artGroupWorkerRunning = true;
			RunNextArtGroup();
		}
	}

	private void RunNextArtGroup()
	{
		if (_artGroupQueue.Count == 0)
		{
			_artGroupWorkerRunning = false;
			ArtGroupLoadProgress?.Invoke(0, "");
			return;
		}
		string artGroup = _artGroupQueue.Dequeue();
		string gameMain = _settings.GameDirectoryMain;
		System.Windows.Threading.Dispatcher dispatcher = System.Windows.Application.Current.Dispatcher;
		ArtGroupLoadProgress?.Invoke(_artGroupPending.Count, artGroup);
		System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
		Task.Run(() =>
		{
			List<MeshData>? data = null;
			Exception? error = null;
			try
			{
				data = LoadArtMeshes(artGroup, gameMain);
			}
			catch (Exception ex)
			{
				error = ex;
			}
			dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, (Action)delegate
			{
				FinishArtGroupLoad(artGroup, data, error, sw.ElapsedMilliseconds);
				RunNextArtGroup();
			});
		});
	}

	private void FinishArtGroupLoad(string artGroup, List<MeshData>? data, Exception? error, long ms)
	{
		_artGroupPending.Remove(artGroup);
		if (_disposedForAsync)
		{
			return;
		}
		Mesh? mesh = null;
		bool transient = false;
		if (error != null)
		{
			transient = error is IOException || error is UnauthorizedAccessException;
			Log.Warn("Failed to resolve art group '" + artGroup + "': " + error.Message);
		}
		else if (data != null && data.Count > 0)
		{
			NoteArtRest(artGroup, data);
			try
			{
				mesh = MeshBuilding.BuildMergedMesh(_factory, data, artGroup);
				NoteArtSkin(artGroup, data);
			}
			catch (Exception ex)
			{
				Log.Warn("Art group '" + artGroup + "' mesh upload failed: " + ex.Message);
			}
		}
		if (!transient)
		{
			_artGroupMeshCache[artGroup] = mesh;
		}
		Log.Info($"Art group '{artGroup}' loaded in background in {ms} ms ({(mesh.HasValue ? "mesh ok" : "no mesh")}).");
		foreach (Spawner s in _markers.Keys.Where((Spawner k) => string.Equals(MapKit.PreviewArt(k), artGroup, StringComparison.OrdinalIgnoreCase)).ToList())
		{
			OnSpawnerChanged(s);
		}
	}

	private bool _disposedForAsync;

	// ------------------------------------------------------------------ level collision overlay

	private readonly Dictionary<string, List<ModelInstance>> _collisionInstances = new Dictionary<string, List<ModelInstance>>(StringComparer.OrdinalIgnoreCase);

	private readonly List<Mesh> _collisionMeshes = new List<Mesh>();

	private bool _collisionVisible;

	public bool CollisionOverlayVisible => _collisionVisible;

	public IReadOnlyCollection<string> CollisionLevels => _collisionInstances.Keys;

	private static readonly ColorVect CollisionColor = ColorVect.FromRgb24(0x36C8E0);

	/// <summary>Adds the collision of one level as a wireframe-style mesh: every triangle's rim (a band 3 cm wide, lifted 1.5 cm
	/// off both faces), so walls / seals / pipeline boxes show as outlines without hiding the render geometry.</summary>
	public void AddCollisionLevel(string level, float[] tris, int triCount)
	{
		RemoveCollisionLevel(level);
		_collisionTris[level] = (tris, triCount);
		_surfaceDirty = true;
		List<ModelInstance> list = new List<ModelInstance>();
		const int TrisPerChunk = 30000;
		for (int start = 0; start < triCount; start += TrisPerChunk)
		{
			int n = Math.Min(TrisPerChunk, triCount - start);
			Mesh? mesh = BuildCollisionBandMesh(tris, start, n, level + "-collision");
			if (!mesh.HasValue)
			{
				continue;
			}
			_collisionMeshes.Add(mesh.Value);
			ModelInstance inst = _factory.ObjectBuilder.CreateModelInstance(mesh.Value, null, null, null, null, (level + "-collision").AsSpan());
			inst.Shade(DefaultMaterialShadingStyle.Plain3D);
			inst.Paint(CollisionColor);
			if (_collisionVisible && !_colEditActive)
			{
				_scene.Add(inst);
			}
			list.Add(inst);
		}
		_collisionInstances[level] = list;
		Log.Info($"Collision overlay: {level}: {triCount:N0} collision triangles ({list.Count} chunk(s)).");
	}

	/// <summary>Wireframe-looking mesh of collision triangles: each triangle becomes a 3 cm rim band, lifted 1.5 cm on both sides
	/// (no line primitives in TinyFFR). null when nothing drawable.</summary>
	private Mesh? BuildCollisionBandMesh(float[] tris, int start, int n, string name, float lift = 0.015f)
	{
		MeshVertex[] verts = new MeshVertex[n * 12];
		VertexTriangle[] idx = new VertexTriangle[n * 12];
		int vi = 0;
		int ti = 0;
		for (int t = 0; t < n; t++)
		{
			int o = (start + t) * 9;
			Vector3 a = new Vector3(tris[o], tris[o + 1], tris[o + 2]);
			Vector3 b = new Vector3(tris[o + 3], tris[o + 4], tris[o + 5]);
			Vector3 c = new Vector3(tris[o + 6], tris[o + 7], tris[o + 8]);
			Vector3 nrm = Vector3.Cross(b - a, c - a);
			float area2 = nrm.Length();
			if (!(area2 > 1E-8f) || !MeshBuilding.IsValidVertex(a) || !MeshBuilding.IsValidVertex(b) || !MeshBuilding.IsValidVertex(c))
			{
				continue;
			}
			nrm /= area2;
			float perim = (b - a).Length() + (c - b).Length() + (a - c).Length();
			float inradius = area2 / perim;
			float band = MathF.Min(0.03f, inradius * 0.45f);
			float k = 1f - band / MathF.Max(inradius, 1E-4f);
			Vector3 ctr = (a + b + c) / 3f;
			Vector3 ia = ctr + (a - ctr) * k;
			Vector3 ib = ctr + (b - ctr) * k;
			Vector3 ic = ctr + (c - ctr) * k;
			for (int side = 0; side < 2; side++)
			{
				Vector3 off = nrm * (side == 0 ? lift : -lift);
				Direction dn = Direction.FromVector3PreNormalized(side == 0 ? nrm : -nrm);
				Direction tg = dn.AnyOrthogonal();
				Direction bt = dn.Cross(tg);
				int b0 = vi;
				foreach (Vector3 q0 in new[] { a, b, c, ia, ib, ic })
				{
					Vector3 q = q0 + off;
					verts[vi++] = new MeshVertex(new Location(q.X, q.Y, q.Z), new XYPair<float>(0f, 0f), tg, bt, dn);
				}
				for (int e = 0; e < 3; e++)
				{
					int o0 = b0 + e;
					int o1 = b0 + (e + 1) % 3;
					int i0 = b0 + 3 + e;
					int i1 = b0 + 3 + (e + 1) % 3;
					if (side == 0)
					{
						idx[ti++] = new VertexTriangle(o0, o1, i1);
						idx[ti++] = new VertexTriangle(o0, i1, i0);
					}
					else
					{
						idx[ti++] = new VertexTriangle(o0, i1, o1);
						idx[ti++] = new VertexTriangle(o0, i0, i1);
					}
				}
			}
		}
		if (ti == 0)
		{
			return null;
		}
		Mesh made = _factory.AssetLoader.MeshBuilder.CreateMesh(verts.AsSpan(0, vi), idx.AsSpan(0, ti), new MeshCreationConfig
		{
			Name = name.AsSpan()
		});
		return Mirror.Keep(made, verts.AsSpan(0, vi), idx.AsSpan(0, ti), name);
	}

	// ------------------------------------------------------------------ prop collision overlay (spawned props: their actor's Havok shapes)

	/// <summary>Loads an art group's collision (actor space, 9 floats per triangle; Count 0 = the actor has none). Set by the main window.</summary>
	public static Func<string, Task<(float[] Tris, int Count)?>>? PropCollisionLoader;

	private static readonly ColorVect PropCollisionColor = ColorVect.FromRgb24(0xFF9A2E);

	private static readonly ColorVect PropCollisionSelectedColor = ColorVect.FromRgb24(0xFFE23A);

	private readonly Dictionary<string, Mesh?> _propColMesh = new Dictionary<string, Mesh?>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, int> _propColCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

	private readonly HashSet<string> _propColLoading = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<Spawner, (ModelInstance Inst, string Art)> _propColInst = new Dictionary<Spawner, (ModelInstance, string)>();

	/// <summary>(art group) - its collision finished loading (the inspector badge refreshes).</summary>
	public event Action<string>? PropCollisionLoaded;

	/// <summary>Collision triangles of an art group's actor: null = not loaded yet / loading, 0 = none, -1 = could not be read.</summary>
	public int? PropCollisionTriangles(string art)
	{
		return _propColCount.TryGetValue(art, out int n) ? n : null;
	}

	/// <summary>Starts loading an art group's collision (for the inspector badge) even while the overlay is off.</summary>
	public void RequestPropCollision(string art)
	{
		if (string.IsNullOrEmpty(art) || art.StartsWith('=') || _propColCount.ContainsKey(art) || _propColLoading.Contains(art) || PropCollisionLoader == null)
		{
			return;
		}
		_propColLoading.Add(art);
		System.Windows.Threading.Dispatcher dispatcher = System.Windows.Application.Current.Dispatcher;
		PropCollisionLoader(art).ContinueWith(t =>
		{
			(float[] Tris, int Count)? r = t.IsCompletedSuccessfully ? t.Result : null;
			dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, (Action)delegate
			{
				_propColLoading.Remove(art);
				if (_disposedForAsync)
				{
					return;
				}
				Mesh? mesh = null;
				if (r.HasValue && r.Value.Count > 0)
				{
					try
					{
						mesh = BuildCollisionBandMesh(r.Value.Tris, 0, Math.Min(r.Value.Count, 200000), art + "-propcollision");
					}
					catch (Exception ex)
					{
						Log.Warn("Prop collision mesh for '" + art + "' failed: " + ex.Message);
					}
				}
				_propColMesh[art] = mesh;
				_propColCount[art] = r.HasValue ? r.Value.Count : -1;
				foreach (Spawner s in _markers.Keys.Where(k => string.Equals(k.ArtGroup, art, StringComparison.OrdinalIgnoreCase)).ToList())
				{
					UpdatePropCollision(s);
				}
				PropCollisionLoaded?.Invoke(art);
			});
		});
	}

	private void RemovePropCollision(Spawner s)
	{
		if (_propColInst.Remove(s, out var e))
		{
			_scene.Remove(e.Inst);
			e.Inst.Dispose();
		}
	}

	/// <summary>Creates / moves / recolours / removes the collision overlay of one spawner (called on add, change, drag and remove).</summary>
	public void UpdatePropCollision(Spawner s)
	{
		string art = s.ArtGroup ?? "";
		if (!_collisionVisible || _colEditActive || art.Length == 0 || !_markers.ContainsKey(s))
		{
			RemovePropCollision(s);
			return;
		}
		if (!_propColMesh.TryGetValue(art, out Mesh? mesh))
		{
			RemovePropCollision(s);
			RequestPropCollision(art);
			return;
		}
		if (!mesh.HasValue)
		{
			RemovePropCollision(s);
			return;
		}
		if (!_propColInst.TryGetValue(s, out var e) || !string.Equals(e.Art, art, StringComparison.OrdinalIgnoreCase))
		{
			RemovePropCollision(s);
			ModelInstance inst = _factory.ObjectBuilder.CreateModelInstance(mesh.Value, null, null, null, null, (s.SpawnerName + "-collision").AsSpan());
			inst.Shade(DefaultMaterialShadingStyle.Plain3D);
			_scene.Add(inst);
			e = (inst, art);
			_propColInst[s] = e;
		}
		Vector3 sc = s.Scale;
		e.Inst.SetTransform(new Transform(new Vect(s.Position.X, s.Position.Y, s.Position.Z), s.EffectiveRotationQuaternion, new Vect(sc.X, sc.Y, sc.Z)));
		e.Inst.Paint(_document.Selection.Contains(s) ? PropCollisionSelectedColor : PropCollisionColor);
	}

	/// <summary>Selection changed: selected props' collision turns yellow.</summary>
	public void RefreshPropCollisionColors()
	{
		foreach (KeyValuePair<Spawner, (ModelInstance Inst, string Art)> kv in _propColInst)
		{
			kv.Value.Inst.Paint(_document.Selection.Contains(kv.Key) ? PropCollisionSelectedColor : PropCollisionColor);
		}
	}

	private void SetPropCollisionVisible(bool visible)
	{
		if (!visible)
		{
			foreach (Spawner s in _propColInst.Keys.ToList())
			{
				RemovePropCollision(s);
			}
			return;
		}
		foreach (Spawner s in _markers.Keys.ToList())
		{
			UpdatePropCollision(s);
		}
	}

	public void RemoveCollisionLevel(string level)
	{
		DropOther(level);
		_otherTris.Remove(level);
		_collisionTris.Remove(level);
		_surfaceDirty = true;
		if (!_collisionInstances.Remove(level, out var list))
		{
			return;
		}
		foreach (ModelInstance inst in list)
		{
			if (_collisionVisible && !_colEditActive)
			{
				_scene.Remove(inst);
			}
			inst.Dispose();
		}
	}

	// ------------------------------------------------------------------ Collision edit: the editable collision as GPU chunks (same look as the Collision toggle)

	private bool _colEditActive;

	private readonly Dictionary<string, List<(ModelInstance Inst, Mesh Mesh)>> _colEditChunks = new Dictionary<string, List<(ModelInstance, Mesh)>>();

	/// <summary>While on, the regular Collision toggle's meshes are taken out of the scene (one collision view only); off restores them.</summary>
	public void SetColEditActive(bool on)
	{
		if (on == _colEditActive)
		{
			return;
		}
		_colEditActive = on;
		RefreshOther();
		if (on)
		{
			if (_collisionVisible)
			{
				foreach (List<ModelInstance> list in _collisionInstances.Values)
				{
					foreach (ModelInstance inst in list)
					{
						_scene.Remove(inst);
					}
				}
				SetPropCollisionVisible(false);
			}
		}
		else
		{
			ColEditClear();
			if (_collisionVisible)
			{
				foreach (List<ModelInstance> list in _collisionInstances.Values)
				{
					foreach (ModelInstance inst in list)
					{
						_scene.Add(inst);
					}
				}
				SetPropCollisionVisible(true);
			}
		}
	}

	/// <summary>Replaces the mesh set under key with these triangles (9 floats each, world space). n = 0 removes it.</summary>
	public void ColEditSetChunk(string key, float[] tris, int n, int rgb24, float lift = 0.015f)
	{
		ColEditRemove(key);
		if (n <= 0 || !_colEditActive)
		{
			return;
		}
		List<(ModelInstance, Mesh)> list = new List<(ModelInstance, Mesh)>();
		const int TrisPerChunk = 30000;
		ColorVect col = ColorVect.FromRgb24(rgb24);
		for (int start = 0; start < n; start += TrisPerChunk)
		{
			Mesh? mesh = BuildCollisionBandMesh(tris, start, Math.Min(TrisPerChunk, n - start), "coledit-" + key, lift);
			if (!mesh.HasValue)
			{
				continue;
			}
			ModelInstance inst = _factory.ObjectBuilder.CreateModelInstance(mesh.Value, null, null, null, null, ("coledit-" + key).AsSpan());
			inst.Shade(DefaultMaterialShadingStyle.Plain3D);
			inst.Paint(col);
			_scene.Add(inst);
			list.Add((inst, mesh.Value));
		}
		if (list.Count > 0)
		{
			_colEditChunks[key] = list;
		}
	}

	public void ColEditRemove(string key)
	{
		if (!_colEditChunks.Remove(key, out var list))
		{
			return;
		}
		foreach (var (inst, mesh) in list)
		{
			_scene.Remove(inst);
			inst.Dispose();
			try
			{
				mesh.Dispose();
			}
			catch
			{
			}
		}
	}

	public void ColEditClear()
	{
		foreach (string k in _colEditChunks.Keys.ToList())
		{
			ColEditRemove(k);
		}
	}

	// ------------------------------------------------------------------ non-player collision layers (foliage / micro clutter, water): overlay only

	private static readonly ColorVect OtherCollisionColor = ColorVect.FromRgb24(0xE0902C);
	private readonly Dictionary<string, (float[] Tris, int Count)> _otherTris = new Dictionary<string, (float[], int)>(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, List<ModelInstance>> _otherInstances = new Dictionary<string, List<ModelInstance>>(StringComparer.OrdinalIgnoreCase);
	private bool _otherVisible;

	public void SetOtherCollision(string level, float[] tris, int count)
	{
		DropOther(level);
		_otherTris[level] = (tris, count);
		RefreshOther();
	}

	public void SetOtherCollisionVisible(bool on)
	{
		_otherVisible = on;
		RefreshOther();
	}

	private void DropOther(string level)
	{
		if (_otherInstances.Remove(level, out var list))
		{
			foreach (ModelInstance inst in list)
			{
				try
				{
					_scene.Remove(inst);
					inst.Dispose();
				}
				catch
				{
				}
			}
		}
	}

	/// <summary>Builds / drops the orange non-player collision meshes so they exist only while the Collision overlay and the Other toggle are on (and the Collision edit mode is not).</summary>
	private void RefreshOther()
	{
		bool want = _otherVisible && _collisionVisible && !_colEditActive;
		foreach (var kv in _otherTris.ToList())
		{
			bool has = _otherInstances.ContainsKey(kv.Key);
			if (!want)
			{
				DropOther(kv.Key);
				continue;
			}
			if (has)
			{
				continue;
			}
			List<ModelInstance> list = new List<ModelInstance>();
			const int TrisPerChunk = 30000;
			for (int start = 0; start < kv.Value.Count; start += TrisPerChunk)
			{
				Mesh? mesh = BuildCollisionBandMesh(kv.Value.Tris, start, Math.Min(TrisPerChunk, kv.Value.Count - start), kv.Key + "-other-collision");
				if (!mesh.HasValue)
				{
					continue;
				}
				_collisionMeshes.Add(mesh.Value);
				ModelInstance inst = _factory.ObjectBuilder.CreateModelInstance(mesh.Value, null, null, null, null, (kv.Key + "-other-collision").AsSpan());
				inst.Shade(DefaultMaterialShadingStyle.Plain3D);
				inst.Paint(OtherCollisionColor);
				_scene.Add(inst);
				list.Add(inst);
			}
			_otherInstances[kv.Key] = list;
		}
	}

	public void SetCollisionOverlayVisible(bool visible)
	{
		if (visible == _collisionVisible)
		{
			return;
		}
		_collisionVisible = visible;
		RefreshOther();
		if (_colEditActive)
		{
			return;      // Collision edit shows its own meshes; the regular ones come back when it ends
		}
		foreach (List<ModelInstance> list in _collisionInstances.Values)
		{
			foreach (ModelInstance inst in list)
			{
				if (visible)
				{
					_scene.Add(inst);
				}
				else
				{
					_scene.Remove(inst);
				}
			}
		}
		SetPropCollisionVisible(visible);
	}

	// ------------------------------------------------------------------ pivot / center

	/// <summary>Bounds of the current spawner selection (marker positions).</summary>
	public (Vector3 Center, int Count) SelectionCenter()
	{
		Vector3 sum = Vector3.Zero;
		int n = 0;
		foreach (Spawner s in _document.Selection)
		{
			sum += s.Position;
			n++;
		}
		return (n > 0 ? sum / n : Vector3.Zero, n);
	}

	/// <summary>Frames a world box (hierarchy double-click on a folder / level).</summary>
	public void FrameBox(Vector3 min, Vector3 max)
	{
		Vector3 c = (min + max) * 0.5f;
		float r = MathF.Max((max - min).Length() * 0.5f, 1f);
		CameraController.Frame(new Location(c.X, c.Y, c.Z), r);
	}
	/// <summary>Every spawner marker and level item under a pixel, nearest first (Unity click-cycling).</summary>
	public List<object> RaycastAll(int x, int y)
	{
		var (o, d) = RayFromSurface(x, y);
		List<(float T, object O)> hits = new List<(float, object)>();
		foreach (KeyValuePair<Spawner, MarkerEntry> kv in _markers)
		{
			Spawner s = kv.Key;
			if (IsSpawnerHidden(s) || IsSpawnerLocked(s))
			{
				continue;
			}
			Vector3 sc = s.Scale * kv.Value.BaseScale;
			float r = Math.Clamp(MathF.Max(MathF.Max(MathF.Abs(sc.X), MathF.Abs(sc.Y)), MathF.Abs(sc.Z)) * 0.35f, 0.25f, 2f);
			Vector3 v = s.Position - o;
			float t = Vector3.Dot(v, d);
			if (t >= 0f && (v - d * t).LengthSquared() <= r * r)
			{
				hits.Add((t, s));
			}
		}
		int items = 0;
		foreach (MapItem it in _mapItems)
		{
			if (it.Hidden || it.Locked)
			{
				continue;
			}
			float tmin = 0f, tmax = float.MaxValue;
			bool hit = true;
			for (int a = 0; a < 3 && hit; a++)
			{
				float oo = a == 0 ? o.X : a == 1 ? o.Y : o.Z;
				float dd = a == 0 ? d.X : a == 1 ? d.Y : d.Z;
				float mn = a == 0 ? it.BoundsMin.X : a == 1 ? it.BoundsMin.Y : it.BoundsMin.Z;
				float mx = a == 0 ? it.BoundsMax.X : a == 1 ? it.BoundsMax.Y : it.BoundsMax.Z;
				if (MathF.Abs(dd) < 1E-8f)
				{
					hit = oo >= mn && oo <= mx;
					continue;
				}
				float t1 = (mn - oo) / dd, t2 = (mx - oo) / dd;
				if (t1 > t2)
				{
					(t1, t2) = (t2, t1);
				}
				tmin = MathF.Max(tmin, t1);
				tmax = MathF.Min(tmax, t2);
				hit = tmin <= tmax;
			}
			if (hit && tmin < 2000f)
			{
				hits.Add((tmin, it));
				items++;
			}
		}
		hits.Sort((a, b) => a.T.CompareTo(b.T));
		return hits.Take(12).Select(h => h.O).ToList();
	}

	// ------------------------------------------------------------------ map kit: surface index, snap, kind filter (tools/maps editing, )

	private readonly Dictionary<string, (float[] Tris, int Count)> _collisionTris = new Dictionary<string, (float[] Tris, int Count)>(StringComparer.OrdinalIgnoreCase);

	private bool _surfaceDirty = true;

	private MapKit.SurfaceIndex? _collIndex;

	private MapKit.SurfaceIndex? _renderIndex;

	/// <summary>Kinds hidden by the Map &gt; Show filter (box item slots are derived data: hidden by default).</summary>
	private readonly HashSet<SpotKind> _hiddenKinds = new HashSet<SpotKind> { SpotKind.BoxSlot };

	/// <summary>The native 3D window is attached and rendering (false = the viewport draws nothing).</summary>
	public bool WindowAttached => _windowAttached;

	private readonly List<ModelInstance> _gridInst = new List<ModelInstance>();

	private bool _gridWanted = true;

	private bool _gridInScene;

	public bool GroundGridVisible => _gridWanted;

	/// <summary>Shows / hides the ground grid quad and its two axis bars (they are created later in safe mode: the wish is remembered).</summary>
	public void SetGroundGridVisible(bool on)
	{
		_gridWanted = on;
		if (_gridInst.Count == 0 || on == _gridInScene)
		{
			return;
		}
		foreach (ModelInstance g in _gridInst)
		{
			try
			{
				if (on)
				{
					_scene.Add(g);
				}
				else
				{
					_scene.Remove(g);
				}
			}
			catch
			{
			}
		}
		_gridInScene = on;
	}

	public bool CollisionDataLoaded => _collisionTris.Count > 0;

	public bool HasSurfaceData => _collisionTris.Count > 0 || _groundTriangles.Count > 0;

	private bool _indexBuilding;

	/// <summary>Builds the collision / render surface indexes. Up to 2.5 M triangles it is done right here; bigger sets are built on a worker (the Resort Alt+click hung the UI for 21 s building it
	/// synchronously): until it is ready the queries return null and the callers fall back to the render ray pick. Above 6 M render triangles only the collision is indexed.</summary>
	private bool EnsureSurfaceIndex()
	{
		if (!_surfaceDirty)
		{
			return true;
		}
		if (_indexBuilding)
		{
			return false;
		}
		_surfaceDirty = false;
		List<(float[], int)> coll = _collisionTris.Values.Select(v => (v.Tris, v.Count)).ToList();
		long n = _groundTriangles.Count + coll.Sum(x => (long)x.Item2);
		List<(float[], int)> chunks = new List<(float[], int)>();
		{
			const int Chunk = 1_000_000;
			for (int start = 0; start < _groundTriangles.Count; start += Chunk)
			{
				int cnt = Math.Min(Chunk, _groundTriangles.Count - start);
				float[] arr = new float[cnt * 9];
				for (int i = 0; i < cnt; i++)
				{
					var (v0, v1, v2) = _groundTriangles[start + i];
					int o = i * 9;
					arr[o] = v0.X; arr[o + 1] = v0.Y; arr[o + 2] = v0.Z;
					arr[o + 3] = v1.X; arr[o + 4] = v1.Y; arr[o + 5] = v1.Z;
					arr[o + 6] = v2.X; arr[o + 7] = v2.Y; arr[o + 8] = v2.Z;
				}
				chunks.Add((arr, cnt));
			}
		}
		void Build(out MapKit.SurfaceIndex? ci, out MapKit.SurfaceIndex? ri)
		{
			System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
			ci = coll.Count > 0 ? MapKit.SurfaceIndex.Build(coll) : null;
			ri = chunks.Count > 0 ? MapKit.SurfaceIndex.Build(chunks) : null;
			Log.Info($"Surface index: {ci?.TriangleCount ?? 0:N0} collision + {ri?.TriangleCount ?? 0:N0} render triangles in {sw.ElapsedMilliseconds} ms{(n > 2_500_000 ? " (worker thread)" : "")}.");
		}
		if (n <= 2_500_000)
		{
			Build(out _collIndex, out _renderIndex);
			return true;
		}
		_indexBuilding = true;
		System.Windows.Threading.Dispatcher disp = System.Windows.Application.Current.Dispatcher;
		Log.Info($"Surface index: building {n:N0} triangles on a worker thread (picks fall back to the render ray meanwhile).");
		Task.Run(() =>
		{
			try
			{
				Build(out MapKit.SurfaceIndex? ci, out MapKit.SurfaceIndex? ri);
				disp.BeginInvoke((Action)(() =>
				{
					_collIndex = ci;
					_renderIndex = ri;
					_indexBuilding = false;
					SurfaceIndexReady?.Invoke();
				}));
			}
			catch (Exception ex)
			{
				Log.Error("Surface index build failed: " + ex);
				disp.BeginInvoke((Action)(() => _indexBuilding = false));
			}
		});
		return false;
	}

	public event Action? SurfaceIndexReady;

	public bool SurfaceIndexBuilding => _indexBuilding;

	/// <summary>Starts (or finishes) building the surface indexes now, e.g. right after a map was loaded, so the first Shift+W / Alt+click does not wait for it.</summary>
	public void PrepareSurfaceIndex() => EnsureSurfaceIndex();

	public string SurfaceIndexInfo => $"collision index {(_collIndex != null ? _collIndex.TriangleCount.ToString("N0") + " tris" : "none")}, render index {(_renderIndex != null ? _renderIndex.TriangleCount.ToString("N0") + " tris" : "none")}, building {_indexBuilding}, dirty {_surfaceDirty}";

	/// <summary>Highest surface within [y - down, y + up] under (x, z): level collision when loaded (what the game's ray hits), else the imported render geometry.</summary>
	public float? SurfaceBelow(float x, float y, float z, float up, float down, out bool fromCollision)
	{
		EnsureSurfaceIndex();
		fromCollision = false;
		float? h = _collIndex?.Down(x, y, z, up, down);
		if (h.HasValue)
		{
			fromCollision = true;
			return h;
		}
		return _renderIndex?.Down(x, y, z, up, down);
	}

	public float? SurfaceProbe(float x, float y, float z, float up, float down) => SurfaceBelow(x, y, z, up, down, out _);

	/// <summary>Any ray against the surfaces (collision first, else render geometry).</summary>
	public int RayColl, RayRender;

	public (float T, Vector3 N)? SurfaceRay(Vector3 o, Vector3 d, float maxT)
	{
		EnsureSurfaceIndex();
		var h = _collIndex?.Ray(o, d, maxT);
		if (h.HasValue)
		{
			RayColl++;
			return h;
		}
		var r = _renderIndex?.Ray(o, d, maxT);
		if (r.HasValue)
		{
			RayRender++;
		}
		return r;
	}

	/// <summary>Drops markers onto the surface under them (start 25 cm above, like the ext's ray; first surface below). The marker ends ON the
	/// surface for every kind: the game adds its own per-kind lift (MapKit.Lift) and the preview draws the same.</summary>
	public (int Moved, int Missed, bool Collision) SnapToSurface(IEnumerable<Spawner> spawners)
	{
		List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)> edits = new List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)>();
		int missed = 0;
		bool coll = false;
		foreach (Spawner s in spawners.ToList())
		{
			if (MapKit.Classify(s) == SpotKind.BoxSlot)
			{
				continue;
			}
			float? h = SurfaceBelow(s.Position.X, s.Position.Y, s.Position.Z, 0.25f, 60f, out bool fromColl);
			if (!h.HasValue)
			{
				missed++;
				continue;
			}
			coll |= fromColl;
			if (MathF.Abs(h.Value - s.Position.Y) < 0.0005f)
			{
				continue;
			}
			edits.Add((s, s.Position, s.RotationEuler, s.Scale, s.SourceRotationQuaternion));
			s.Position = new Vector3(s.Position.X, h.Value, s.Position.Z);
			_document.NotifyChanged(s);
		}
		if (edits.Count > 0)
		{
			_document.RecordTransformEdits(edits);
		}
		return (edits.Count, missed, coll);
	}

	/// <summary>Collision triangles for snapping / the map check only (no GPU meshes).</summary>
	public void AddCollisionSurface(string level, float[] tris, int count)
	{
		if (_collisionInstances.ContainsKey(level))
		{
			return;
		}
		_collisionTris[level] = (tris, count);
		_surfaceDirty = true;
	}

	public bool IsKindHidden(SpotKind k) => _hiddenKinds.Contains(k);

	public void SetKindHidden(SpotKind kind, bool hidden)
	{
		if (hidden ? !_hiddenKinds.Add(kind) : !_hiddenKinds.Remove(kind))
		{
			return;
		}
		foreach (Spawner s in _markers.Keys.ToList())
		{
			if (MapKit.Classify(s) == kind)
			{
				SetSpawnerHidden(s, hidden);
			}
		}
	}

	// ------------------------------------------------------------------ opened supply crate (Edit loot slots)

	private Mesh? _crateBaseMesh;

	private Mesh? _crateLidMesh;

	private readonly List<ModelInstance> _openCrate = new List<ModelInstance>();

	/// <summary>The NR crate with its lid open (nrbox.c plays the 'open' clip: the lid turns ~70 degrees about its back edge, hinge (0, 0.440, -0.247), quat x -0.574 w 0.819 at the last frame).
	/// The actor's body mesh holds box and lid together (skinned), so the lid is cut off by height: triangles whose centre is above the hinge line (0.445 m). Heuristic, unverified in game.</summary>
	public bool ShowOpenCrate(Spawner box)
	{
		HideOpenCrate();
		try
		{
			if (_crateBaseMesh == null)
			{
				List<MeshData> data = LoadArtGroupMeshData(MapKit.CrateArt, _settings.GameDirectoryMain);
				if (data.Count == 0)
				{
					return false;
				}
				List<MeshData> baseParts = new List<MeshData>();
				List<MeshData> lidParts = new List<MeshData>();
				foreach (MeshData m in data)
				{
					MeshData b = new MeshData { Name = m.Name, Vertices = m.Vertices };
					MeshData l = new MeshData { Name = m.Name + "-lid", Vertices = m.Vertices };
					bool body = m.Name.Contains("base", StringComparison.OrdinalIgnoreCase);
					for (int i = 0; i + 2 < m.Indices.Count; i += 3)
					{
						int a = m.Indices[i], c = m.Indices[i + 1], d = m.Indices[i + 2];
						bool lid = body && (m.Vertices[a].Y + m.Vertices[c].Y + m.Vertices[d].Y) / 3f > 0.445f;
						MeshData t = lid ? l : b;
						t.Indices.Add(a);
						t.Indices.Add(c);
						t.Indices.Add(d);
					}
					baseParts.Add(b);
					if (l.Indices.Count > 0)
					{
						lidParts.Add(l);
					}
				}
				_crateBaseMesh = MeshBuilding.BuildMergedMesh(_factory, baseParts, "open-crate-base");
				_crateLidMesh = lidParts.Count > 0 ? MeshBuilding.BuildMergedMesh(_factory, lidParts, "open-crate-lid") : null;
			}
			Matrix4x4 world = Matrix4x4.CreateFromQuaternion(box.EffectiveRotationQuaternion) * Matrix4x4.CreateTranslation(box.Position);
			Vector3 hinge = new Vector3(0f, 0.440f, -0.247f);
			Matrix4x4 lidLocal = Matrix4x4.CreateTranslation(-hinge) * Matrix4x4.CreateRotationX(-70f * MathF.PI / 180f) * Matrix4x4.CreateTranslation(hinge);
			void Add(Mesh mesh, Matrix4x4 m, int rgb)
			{
				ModelInstance inst = _factory.ObjectBuilder.CreateModelInstance(mesh, null, null, null, null, "open-crate".AsSpan());
				inst.Shade(DefaultMaterialShadingStyle.Plain3D);
				inst.Paint(ColorVect.FromRgb24(rgb));
				inst.PlaceAt(in m);
				_scene.Add(inst);
				_openCrate.Add(inst);
			}
			Add(_crateBaseMesh.Value, world, 0x8A6A3A);
			if (_crateLidMesh.HasValue)
			{
				Add(_crateLidMesh.Value, lidLocal * world, 0xA88650);
			}
			return true;
		}
		catch (Exception ex)
		{
			Log.Warn("Open crate preview failed: " + ex.Message);
			HideOpenCrate();
			return false;
		}
	}

	public void HideOpenCrate()
	{
		foreach (ModelInstance inst in _openCrate)
		{
			try
			{
				_scene.Remove(inst);
				inst.Dispose();
			}
			catch
			{
			}
		}
		_openCrate.Clear();
	}

	// ------------------------------------------------------------------ geometry edit (pick / highlight / hide triangles)

	private ModelInstance? _geoHi;

	private readonly HashSet<ModelInstance> _geoOut = new HashSet<ModelInstance>();

	/// <summary>Nearest triangle of the visible level geometry under a surface pixel: (item, submesh, triangle index).</summary>
	public (MapItem Item, MeshData Mesh, int Tri)? PickTriangle(int x, int y)
	{
		var (origin, dir) = RayFromSurface(x, y);
		(MapItem, MeshData, int)? best = null;
		float bestT = float.MaxValue;
		List<(float T, MapItem I)> cand = new List<(float, MapItem)>();
		foreach (MapItem it in _mapItems)
		{
			if (it.Hidden)
			{
				continue;
			}
			float t0 = 0f, t1 = float.MaxValue;
			bool hit = true;
			for (int a = 0; a < 3 && hit; a++)
			{
				float o = a == 0 ? origin.X : a == 1 ? origin.Y : origin.Z, d = a == 0 ? dir.X : a == 1 ? dir.Y : dir.Z;
				float mn = (a == 0 ? it.BoundsMin.X : a == 1 ? it.BoundsMin.Y : it.BoundsMin.Z) - 0.01f, mx = (a == 0 ? it.BoundsMax.X : a == 1 ? it.BoundsMax.Y : it.BoundsMax.Z) + 0.01f;
				if (MathF.Abs(d) < 1E-9f)
				{
					hit = o >= mn && o <= mx;
					continue;
				}
				float ta = (mn - o) / d, tb = (mx - o) / d;
				if (ta > tb)
				{
					(ta, tb) = (tb, ta);
				}
				t0 = MathF.Max(t0, ta);
				t1 = MathF.Min(t1, tb);
				hit = t0 <= t1;
			}
			if (hit)
			{
				cand.Add((t0, it));
			}
		}
		cand.Sort((a, b) => a.T.CompareTo(b.T));
		int tested = 0;
		foreach (var (tEnter, item) in cand)
		{
			if (tEnter > bestT || ++tested > 96)
			{
				break;
			}
			if (!Matrix4x4.Invert(item.Transform, out Matrix4x4 inv))
			{
				continue;
			}
			Vector3 lo = Vector3.Transform(origin, inv);
			Vector3 ld = Vector3.TransformNormal(dir, inv);
			float sc = ld.Length();
			if (sc < 1E-12f)
			{
				continue;
			}
			ld /= sc;
			foreach (MeshData md in item.Meshes)
			{
				if ((md.Name ?? "").Contains("shadowproxy", StringComparison.OrdinalIgnoreCase))
				{
					continue;   // shadow-map-only submesh lying over the visible wall: cutting it changes shadows, not what players see (supermarket)
				}
				int vc = md.Vertices.Count;
				for (int i = 0; i + 2 < md.Indices.Count; i += 3)
				{
					int a = md.Indices[i], b = md.Indices[i + 1], c = md.Indices[i + 2];
					if ((uint)a >= (uint)vc || (uint)b >= (uint)vc || (uint)c >= (uint)vc || a == b)
					{
						continue;   // degenerate (already cut) triangles are not pickable
					}
					float? t = RayTriangleDoubleSided(lo, ld, md.Vertices[a], md.Vertices[b], md.Vertices[c]);
					if (t.HasValue && t.Value / sc < bestT)
					{
						bestT = t.Value / sc;
						best = (item, md, i / 3);
					}
				}
			}
		}
		return best;
	}

	private Mesh? _geoHiMesh, _geoHovMesh;
	private ModelInstance? _geoHov;

	public void ClearGeoHighlight()
	{
		if (_geoHi.HasValue)
		{
			try
			{
				_scene.Remove(_geoHi.Value);
				_geoHi.Value.Dispose();
				_geoHiMesh?.Dispose();
			}
			catch
			{
			}
			_geoHi = null;
			_geoHiMesh = null;
		}
	}

	public void ClearGeoHover()
	{
		if (_geoHov.HasValue)
		{
			try
			{
				_scene.Remove(_geoHov.Value);
				_geoHov.Value.Dispose();
				_geoHovMesh?.Dispose();
			}
			catch
			{
			}
			_geoHov = null;
			_geoHovMesh = null;
		}
	}

	private (ModelInstance Inst, Mesh Mesh)? BuildGeoTriMesh(MapItem item, MeshData mesh, IEnumerable<int> tris, Dictionary<int, Vector3>? moved, float lift, string name, int rgb)
	{
		MeshData h = new MeshData { Name = name };
		Vector3 P(int vi) => moved != null && moved.TryGetValue(vi, out Vector3 q) ? q : mesh.Vertices[vi];
		foreach (int t in tris)
		{
			Vector3 a = P(mesh.Indices[3 * t]), b = P(mesh.Indices[3 * t + 1]), c = P(mesh.Indices[3 * t + 2]);
			Vector3 n = Vector3.Cross(b - a, c - a);
			n = n.LengthSquared() > 1E-14f ? Vector3.Normalize(n) * lift : Vector3.Zero;
			int o = h.Vertices.Count;
			h.Vertices.Add(a + n); h.Vertices.Add(b + n); h.Vertices.Add(c + n);
			h.Indices.Add(o); h.Indices.Add(o + 1); h.Indices.Add(o + 2);
			h.Indices.Add(o); h.Indices.Add(o + 2); h.Indices.Add(o + 1);   // both faces
		}
		if (h.Indices.Count == 0)
		{
			return null;
		}
		Mesh? mo = MeshBuilding.BuildMergedMesh(_factory, new List<MeshData> { h }, name);
		if (!mo.HasValue)
		{
			return null;
		}
		ModelInstance inst = _factory.ObjectBuilder.CreateModelInstance(mo.Value, null, null, null, null, name.AsSpan());
		inst.Shade(DefaultMaterialShadingStyle.Plain3D);
		inst.Paint(ColorVect.FromRgb24(rgb));
		Matrix4x4 w = item.Transform;
		inst.PlaceAt(in w);
		_scene.Add(inst);
		return (inst, mo.Value);
	}

	/// <summary>Draws the selected triangles of one submesh in orange, lifted 2 cm along their normals. `moved` = live LOCAL positions of some vertices (gizmo drag).</summary>
	public void ShowGeoHighlight(MapItem item, MeshData mesh, IEnumerable<int> tris, Dictionary<int, Vector3>? moved = null)
	{
		ClearGeoHighlight();
		try
		{
			var r = BuildGeoTriMesh(item, mesh, tris, moved, 0.02f, "geo-selection", 0xFF8A00);
			if (r.HasValue)
			{
				_geoHi = r.Value.Inst;
				_geoHiMesh = r.Value.Mesh;
			}
		}
		catch (Exception ex)
		{
			Log.Warn("Geometry selection highlight failed: " + ex.Message);
		}
	}

	/// <summary>The triangle under the cursor, pale and subtle.</summary>
	public void ShowGeoHover(MapItem item, MeshData mesh, int tri)
	{
		ClearGeoHover();
		try
		{
			var r = BuildGeoTriMesh(item, mesh, new[] { tri }, null, 0.03f, "geo-hover", 0xC8F4FF);
			if (r.HasValue)
			{
				_geoHov = r.Value.Inst;
				_geoHovMesh = r.Value.Mesh;
			}
		}
		catch
		{
		}
	}

	/// <summary>Redraws an item without the removed triangles of some of its submeshes (empty = everything back). Reversible.</summary>
	public void RebuildItemWithout(MapItem item, Dictionary<MeshData, HashSet<int>> removed, Dictionary<MeshData, Dictionary<int, Vector3>>? moved = null)
	{
		NoteLiveEdit(item, removed, moved);
		List<MeshData> list = new List<MeshData>();
		foreach (MeshData m in item.Meshes)
		{
			bool hasRm = removed.TryGetValue(m, out HashSet<int>? rm) && rm.Count > 0;
			Dictionary<int, Vector3>? mv = null;
			bool hasMv = moved != null && moved.TryGetValue(m, out mv) && mv.Count > 0;
			if (!hasRm && !hasMv)
			{
				list.Add(m);
				continue;
			}
			MeshData f = new MeshData { Name = m.Name, Vertices = m.Vertices, UVs = m.UVs, Material = m.Material, Streams = m.Streams, MaterialId = m.MaterialId };
			if (hasMv)                                            // morph preview: the moved vertices (LOCAL positions) on a copy of the vertex list
			{
				f.Vertices = new List<Vector3>(m.Vertices);
				foreach (KeyValuePair<int, Vector3> kv in mv!)
				{
					f.Vertices[kv.Key] = kv.Value;
				}
			}
			for (int i = 0; i + 2 < m.Indices.Count; i += 3)
			{
				if (!hasRm || !rm!.Contains(i / 3))
				{
					f.Indices.Add(m.Indices[i]); f.Indices.Add(m.Indices[i + 1]); f.Indices.Add(m.Indices[i + 2]);
				}
			}
			list.Add(f);
		}
		if (DrawMode >= SceneDrawMode.Textured)
		{
			// textured: the per-material part count differs from the instance count: new instances (meshes freed with the map)
			List<MapPart> tparts = BuildParts(list, item.Name);
			foreach (MapPart tp in tparts)
			{
				_mapMeshes.Add(tp.Mesh);
			}
			ReplaceItemInstances(item, tparts);
			CompactMapInstances();
			return;
		}
		List<Mesh> chunks = MeshBuilding.BuildMergedMeshChunks(_factory, list, item.Name, _settings.MaxMeshChunkVertices, null, DrawMode == SceneDrawMode.Wireframe);
		for (int j = 0; j < item.Instances.Count; j++)
		{
			ModelInstance inst = item.Instances[j];
			if (j < chunks.Count)
			{
				inst.SetMesh(chunks[j]);
				if (_geoOut.Remove(inst) && !item.Hidden)
				{
					_scene.Add(inst);
				}
			}
			else if (_geoOut.Add(inst) && !item.Hidden)
			{
				_scene.Remove(inst);
			}
		}
		if (chunks.Count > item.Instances.Count)
		{
			Log.Warn($"{item.Name}: {chunks.Count - item.Instances.Count} mesh chunk(s) could not be shown after the edit.");
		}
	}

	// ------------------------------------------------------------------ detach (movable piece of baked geometry, gizmo-driven preview)

	private ModelInstance? _detachInst;
	private Vector3 _detachPivot;
	private readonly Dictionary<GeoEditEntry, ModelInstance> _detachedStatic = new Dictionary<GeoEditEntry, ModelInstance>();

	/// <summary>Raised while the gizmo drags the detach piece.</summary>
	public event Action? DetachChanged;

	public bool DetachActive => _detachInst.HasValue;

	/// <summary>The selected triangles of one submesh as a separate movable instance (orange), selected in the gizmo. Its position is `pivot` (the rotation point);
	/// the mesh is built around it, so translation = position - pivot and rotation = the instance rotation: p' = R (p - pivot) + pivot + translation.</summary>
	public bool BeginDetach(MapItem item, MeshData mesh, IEnumerable<int> tris, Vector3 pivot)
	{
		EndDetach();
		Mesh? mo = BuildPieceMesh(item, mesh, tris, pivot, "geo-detach");
		if (!mo.HasValue)
		{
			return false;
		}
		ModelInstance inst = _factory.ObjectBuilder.CreateModelInstance(mo.Value, null, null, null, null, "geo-detach".AsSpan());
		inst.Shade(DefaultMaterialShadingStyle.Plain3D);
		inst.Paint(ColorVect.FromRgb24(0xFF8A00));
		inst.SetTransform(new Transform(new Vect(pivot.X, pivot.Y, pivot.Z), Quaternion.Identity, new Vect(1, 1, 1)));
		_scene.Add(inst);
		_gizmo.AddSelectable(inst);
		_detachInst = inst;
		_detachPivot = pivot;
		_livePieces[inst] = (item, mesh, tris.ToArray(), pivot);
		_gizmo.Select(inst);
		return true;
	}

	private Mesh? BuildPieceMesh(MapItem item, MeshData mesh, IEnumerable<int> tris, Vector3 pivot, string name)
	{
		MeshData h = new MeshData { Name = name };
		foreach (int t in tris)
		{
			Vector3 a = Vector3.Transform(mesh.Vertices[mesh.Indices[3 * t]], item.Transform) - pivot;
			Vector3 b = Vector3.Transform(mesh.Vertices[mesh.Indices[3 * t + 1]], item.Transform) - pivot;
			Vector3 c = Vector3.Transform(mesh.Vertices[mesh.Indices[3 * t + 2]], item.Transform) - pivot;
			int o = h.Vertices.Count;
			h.Vertices.Add(a); h.Vertices.Add(b); h.Vertices.Add(c);
			h.Indices.Add(o); h.Indices.Add(o + 1); h.Indices.Add(o + 2);
			h.Indices.Add(o); h.Indices.Add(o + 2); h.Indices.Add(o + 1);   // both faces
		}
		return h.Indices.Count == 0 ? null : MeshBuilding.BuildMergedMesh(_factory, new List<MeshData> { h }, name);
	}

	/// <summary>(translation, rotation) of the piece relative to where it was cut out.</summary>
	public (Vector3 Translation, Quaternion Rotation)? DetachState()
	{
		if (!_detachInst.HasValue)
		{
			return null;
		}
		Location p = _detachInst.Value.Position;
		return (new Vector3(p.X, p.Y, p.Z) - _detachPivot, _detachInst.Value.RotationQuaternion);
	}

	public void SetDetachState(Vector3 translation, Quaternion rotation)
	{
		if (_detachInst.HasValue)
		{
			Vector3 p = _detachPivot + translation;
			_detachInst.Value.SetTransform(new Transform(new Vect(p.X, p.Y, p.Z), rotation, new Vect(1, 1, 1)));
		}
	}

	public void EndDetach()
	{
		if (_detachInst.HasValue)
		{
			try
			{
				_livePieces.Remove(_detachInst.Value);
				_gizmo.RemoveSelectable(_detachInst.Value);
				_scene.Remove(_detachInst.Value);
				_detachInst.Value.Dispose();
			}
			catch
			{
			}
			_detachInst = null;
		}
	}

	/// <summary>The committed pieces of the detach edits, drawn at their moved pose (the original triangles are hidden by RebuildItemWithout).</summary>
	public void ShowDetachedStatic(GeoEditEntry g, MapItem item, MeshData mesh)
	{
		HideDetachedStatic(g);
		Vector3 pivot = new Vector3(g.Pivot[0], g.Pivot[1], g.Pivot[2]);
		Mesh? mo = BuildPieceMesh(item, mesh, g.Tris, pivot, "geo-detached");
		if (!mo.HasValue)
		{
			return;
		}
		ModelInstance inst = _factory.ObjectBuilder.CreateModelInstance(mo.Value, null, null, null, null, "geo-detached".AsSpan());
		inst.Shade(DefaultMaterialShadingStyle.Plain3D);
		inst.Paint(ColorVect.FromRgb24(0xC87A2A));
		Vector3 p = pivot + new Vector3(g.Translation[0], g.Translation[1], g.Translation[2]);
		inst.SetTransform(new Transform(new Vect(p.X, p.Y, p.Z), new Quaternion(g.Rotation[0], g.Rotation[1], g.Rotation[2], g.Rotation[3]), new Vect(1, 1, 1)));
		_scene.Add(inst);
		_detachedStatic[g] = inst;
		_livePieces[inst] = (item, mesh, g.Tris.ToArray(), pivot);
	}

	public void HideDetachedStatic(GeoEditEntry g)
	{
		if (_detachedStatic.Remove(g, out ModelInstance inst))
		{
			_livePieces.Remove(inst);
			try
			{
				_scene.Remove(inst);
				inst.Dispose();
			}
			catch
			{
			}
		}
	}

	// ------------------------------------------------------------------ gizmo proxy (Collision edit: the move handle of the selected collision vertices)

	private ModelInstance? _proxyInst;

	/// <summary>Raised while the gizmo drags the proxy handle.</summary>
	public event Action? ProxyChanged;

	public event Action? ProxyDragStarted;

	public event Action? ProxyDragEnded;

	public bool ProxyActive => _proxyInst.HasValue;

	/// <summary>Diagnostics: the handle exists and is the gizmo's selected instance.</summary>
	public bool ProxySelected => _proxyInst.HasValue && _gizmo.SelectedInstance == _proxyInst.Value;

	/// <summary>Geometry edit: while the move handle exists no other pick (spawners, map items) may take the gizmo selection.</summary>
	public bool ProxyModal;

	/// <summary>Level-object editing: the move handle stays the gizmo selection while level items are selected, but clicks still pick (Ctrl+click adds objects).</summary>
	public bool ProxyKeep;

	/// <summary>The handle's current transform (position, rotation, scale) while the gizmo drags it.</summary>
	public void ProxyXform(out Vector3 pos, out Quaternion rot, out Vector3 scl)
	{
		pos = Vector3.Zero;
		rot = Quaternion.Identity;
		scl = Vector3.One;
		if (!_proxyInst.HasValue)
		{
			return;
		}
		ModelInstance m = _proxyInst.Value;
		Location p = m.Position;
		pos = new Vector3(p.X, p.Y, p.Z);
		rot = m.RotationQuaternion;
		Vect sc = m.Scaling;
		scl = new Vector3(sc.X, sc.Y, sc.Z);
	}

	/// <summary>Puts the handle back to identity rotation / scale at pos (after a commit or a selection change).</summary>
	public void ResetProxy(Vector3 pos)
	{
		if (_proxyInst.HasValue && !_gizmo.IsDragging)
		{
			// A fresh handle every time: that is the path that always worked ("it works once, right after opening"). Re-using the dragged instance (SetTransform on
			// it + Select) left the gizmo with the handles of the finished drag.
			BeginProxy(pos);
		}
		else if (_proxyInst.HasValue)
		{
			Log.Info("Handle: reset skipped (gizmo still dragging)");
		}
	}

	/// <summary>A small yellow octahedron at `pos` that carries the translate gizmo; the caller reads ProxyPosition while it is dragged.</summary>
	public bool BeginProxy(Vector3 pos)
	{
		EndProxy();
		MeshData h = new MeshData { Name = "col-proxy" };
		float r = 0.09f;
		Vector3[] v = { new Vector3(r, 0, 0), new Vector3(-r, 0, 0), new Vector3(0, r, 0), new Vector3(0, -r, 0), new Vector3(0, 0, r), new Vector3(0, 0, -r) };
		foreach (Vector3 p in v)
		{
			h.Vertices.Add(p);
		}
		int[][] f = { new[] { 0, 2, 4 }, new[] { 4, 2, 1 }, new[] { 1, 2, 5 }, new[] { 5, 2, 0 }, new[] { 4, 3, 0 }, new[] { 1, 3, 4 }, new[] { 5, 3, 1 }, new[] { 0, 3, 5 } };
		foreach (int[] t in f)
		{
			h.Indices.Add(t[0]); h.Indices.Add(t[1]); h.Indices.Add(t[2]);
			h.Indices.Add(t[0]); h.Indices.Add(t[2]); h.Indices.Add(t[1]);
		}
		Mesh? mo = MeshBuilding.BuildMergedMesh(_factory, new List<MeshData> { h }, "col-proxy");
		if (!mo.HasValue)
		{
			return false;
		}
		ModelInstance inst = _factory.ObjectBuilder.CreateModelInstance(mo.Value, null, null, null, null, "col-proxy".AsSpan());
		inst.Shade(DefaultMaterialShadingStyle.Plain3D);
		inst.Paint(ColorVect.FromRgb24(0xFFE23A));
		inst.SetTransform(new Transform(new Vect(pos.X, pos.Y, pos.Z), Quaternion.Identity, new Vect(1, 1, 1)));
		_scene.Add(inst);
		_gizmo.AddSelectable(inst);
		_proxyInst = inst;
		_gizmo.Select(inst);
		return true;
	}

	public Vector3 ProxyPosition
	{
		get
		{
			if (!_proxyInst.HasValue)
			{
				return Vector3.Zero;
			}
			Location p = _proxyInst.Value.Position;
			return new Vector3(p.X, p.Y, p.Z);
		}
	}

	public void SetProxyPosition(Vector3 pos)
	{
		if (_proxyInst.HasValue)
		{
			_proxyInst.Value.SetTransform(new Transform(new Vect(pos.X, pos.Y, pos.Z), Quaternion.Identity, new Vect(1, 1, 1)));
		}
	}

	public void EndProxy()
	{
		if (_proxyInst.HasValue)
		{
			Log.Info($"Handle: removed (gizmo dragging {_gizmo.IsDragging})");
			try
			{
				_gizmo.RemoveSelectable(_proxyInst.Value);
				_scene.Remove(_proxyInst.Value);
				_proxyInst.Value.Dispose();
			}
			catch
			{
			}
			_proxyInst = null;
			_groupProxy = false;
		}
	}

	// ------------------------------------------------------------------ exact surface pick + item rest pose

	/// <summary>The click ray against the COLLISION first (the MP level collision), else the render geometry: (point, normal, fromCollision).</summary>
	public (Vector3 P, Vector3 N, bool Coll)? PickSurface(int x, int y)
	{
		var (o, d) = RayFromSurface(x, y);
		if (!EnsureSurfaceIndex())
		{
			return null;      // a big set is still being indexed on the worker
		}
		var h = _collIndex?.Ray(o, d, 400f);
		if (h.HasValue)
		{
			return (o + d * h.Value.T, h.Value.N, true);
		}
		var r = _renderIndex?.Ray(o, d, 400f);
		return r.HasValue ? (o + d * r.Value.T, r.Value.N, false) : null;
	}

	/// <summary>The cursor in render-surface pixels, as the engine's own input reports it (the same coordinates PickMapItem casts with). The WPF mouse position is in DIPs of the host and
	/// does not match the render buffer when display scaling / the safe-mode render scale differ from 1, which shifted the placement ray away from the pointer.</summary>
	public (int X, int Y) CursorSurface => (_lastMousePosition.X, _lastMousePosition.Y);

	/// <summary>Placement pick under a render-surface pixel: the static COLLISION first, then the level's ground render triangles, then the ground plane under the cursor ray. Never the
	/// render-mesh AABB raycast (foliage cards, scaffolding, view-hidden items sat between the camera and the floor and put the ghost next to the camera, in the air).
	/// Pending = the surface index is rebuilding: callers keep the last position.</summary>
	public (Vector3 P, string Kind, float T, Vector3 O, Vector3 D)? PlacementPick(int x, int y, out bool pending)
	{
		pending = false;
		var (o, d) = RayFromSurface(x, y);
		if (!EnsureSurfaceIndex())
		{
			pending = true;
			return null;
		}
		const float Near = 0.25f;
		var h = _collIndex?.Ray(o, d, 600f, 0.03f) ?? _collIndex?.Ray(o, d, 600f);     // first the surfaces a player stands on (>= 3 cm2: no grass / leaf micro triangles), then anything
		if (h.HasValue && h.Value.T >= Near)
		{
			return (o + d * h.Value.T, "collision", h.Value.T, o, d);
		}
		var r = _renderIndex?.Ray(o, d, 600f);
		if (r.HasValue && r.Value.T >= Near)
		{
			return (o + d * r.Value.T, "render-ground", r.Value.T, o, d);
		}
		Vector3 pivot = GetSpawnPosition();
		if (MathF.Abs(d.Y) > 1E-4f)
		{
			float tp = (pivot.Y - o.Y) / d.Y;
			if (tp > Near && tp < 500f)
			{
				return (o + d * tp, "ground-plane", tp, o, d);
			}
		}
		return null;
	}

	private readonly Dictionary<string, (Quaternion Q, float Lift)> _artRest = new Dictionary<string, (Quaternion, float)>(StringComparer.OrdinalIgnoreCase);

	/// <summary>Rest pose of an item art: tall, thin arts (held bottles, bombs, blades, bats: long axis = Y) lie on their side like the pickup on the ground; flat ones stay.</summary>
	private void NoteArtRest(string art, List<MeshData> data)
	{
		Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
		foreach (MeshData m in data)
		{
			foreach (Vector3 v in m.Vertices)
			{
				lo = Vector3.Min(lo, v);
				hi = Vector3.Max(hi, v);
			}
		}
		if (lo.X > hi.X)
		{
			return;
		}
		NoteArtBox(art, lo, hi);
		Vector3 e = hi - lo;
		Quaternion q = Quaternion.Identity;
		if (MapKit.RestOverride.TryGetValue(art, out Quaternion ov))
		{
			q = ov;
		}
		else if (MapKit.RestLies(art) && e.Y > 0.12f && e.Y > 1.3f * MathF.Max(e.X, e.Z))
		{
			q = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2f);
		}
		float minY = float.MaxValue;
		for (int i = 0; i < 8; i++)
		{
			Vector3 c = new Vector3((i & 1) == 0 ? lo.X : hi.X, (i & 2) == 0 ? lo.Y : hi.Y, (i & 4) == 0 ? lo.Z : hi.Z);
			minY = MathF.Min(minY, Vector3.Transform(c, q).Y);
		}
		_artRest[art] = (q, q == Quaternion.Identity ? 0f : -minY);
	}

	/// <summary>True when the marker is drawn with its real art mesh (not the placeholder cube).</summary>
	public bool MarkerHasArt(Spawner s) => _markers.TryGetValue(s, out var e) && e.UsesArtGroupMesh;

	public (Quaternion Q, float Lift) RestOf(Spawner s)
	{
		SpotKind k = MapKit.Classify(s);
		if (k != SpotKind.SpotItem && k != SpotKind.ItemSpot && k != SpotKind.LootSpot && MapKit.SlotIndexOf(s) < 0)
		{
			return (Quaternion.Identity, 0f);
		}
		return _artRest.TryGetValue(MapKit.PreviewArt(s), out var r) ? r : (Quaternion.Identity, 0f);
	}

	// ------------------------------------------------------------------ MP-added collision (seals) drawn as red boxes

	private sealed class SealMarker
	{
		public string Id = "";
		public ModelInstance Inst;
		public bool InScene;
		public bool Hidden;
	}

	private readonly List<SealMarker> _seals = new List<SealMarker>();

	private bool _sealsVisible = true;

	public void ClearSeals()
	{
		foreach (SealMarker s in _seals)
		{
			try
			{
				if (s.InScene)
				{
					_scene.Remove(s.Inst);
				}
				s.Inst.Dispose();
			}
			catch
			{
			}
		}
		_seals.Clear();
	}

	public void AddSeal(string id, float[] tris, int count)
	{
		Mesh? m = BuildCollisionBandMesh(tris, 0, count, "seal-" + id);
		if (!m.HasValue)
		{
			return;
		}
		ModelInstance inst = _factory.ObjectBuilder.CreateModelInstance(m.Value, null, null, null, null, ("seal-" + id).AsSpan());
		inst.Shade(DefaultMaterialShadingStyle.Plain3D);
		inst.Paint(ColorVect.FromRgb24(0xFF2828));
		SealMarker s = new SealMarker { Id = id, Inst = inst };
		_seals.Add(s);
		RefreshSeal(s);
	}

	private void RefreshSeal(SealMarker s)
	{
		bool want = _sealsVisible && !s.Hidden;
		if (want && !s.InScene)
		{
			_scene.Add(s.Inst);
			s.InScene = true;
		}
		else if (!want && s.InScene)
		{
			_scene.Remove(s.Inst);
			s.InScene = false;
		}
	}

	public void SetSealsVisible(bool on)
	{
		_sealsVisible = on;
		foreach (SealMarker s in _seals)
		{
			RefreshSeal(s);
		}
	}

	public void SetSealHidden(string id, bool hidden)
	{
		foreach (SealMarker s in _seals.Where(x => x.Id == id))
		{
			s.Hidden = hidden;
			RefreshSeal(s);
		}
	}

	public (float[] Tris, int Count)? CollisionOf(string level) => _collisionTris.TryGetValue(level, out var c) ? c : null;
}
